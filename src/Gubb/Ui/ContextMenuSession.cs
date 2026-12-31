using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Compilation;
using Gubb.Ui;

namespace Gubb.Ui;

internal sealed record MenuAction(string Label, bool Enabled, Action? Invoke, MenuAction[]? Children = null,
    bool IsChecked = false, bool IsSeparator = false, bool IsCheckable = false)
{
    internal bool IsSubmenu => Children is not null;
}

internal enum MenuRoute { ContinueContent, Consumed, SubmenuOpened, Dismissed, DismissedContinueNative, Invoke, PreviousHeader, NextHeader }
internal readonly record struct MenuRouteResult(MenuRoute Route, Action? Action = null, long SessionVersion = 0);
internal enum MenuInvocation { Pointer, Keyboard }
internal enum MenuOpenResult { Opened, Busy, Unavailable, InvalidTarget, NoItems, InsufficientRoom }
internal sealed record MenuOperationContext(ControlCoordinator MainCoordinator, LogicalBounds ContentBounds,
    bool GeometryKnown, long GeometryRevision, MenuInvocation Invocation, double PointerX, double PointerY,
    Func<OverlayHostFacts> ReadHostFacts, Action UpdateMainLayout, Action EndNativeOwnership, Action ReleasePointerCapture,
    Action RequestRepaint, Func<bool>? ValidateOpeningActivation = null, long OperationSerial = 0,
    Func<ControlCoordinator.MenuSuspension, bool>? ValidateOpeningSuspension = null,
    Func<ControlCoordinator.MenuSuspension, ControlCoordinator.MenuHeaderReconcileRetirement>? RetireInvalidMenuTarget = null,
    Func<UiElement?, long, bool>? ValidateOpeningFocus = null,
    Func<LogicalBounds, LogicalBounds?>? ResolvePlacementBounds = null,
    Control? PlacementAnchor = null);

internal sealed class ContextMenuSession : IDisposable
{
    private const double OrdinaryRowHorizontalInset = 4;

    private readonly record struct MenuMetrics(double RowStride, double ButtonFaceHeight, PopupInsets PanePadding,
        double PreferredPaneWidth, double ScrollbarWidth, double SeparatorLeftInset, double SeparatorRightInset,
        double SeparatorHeight, double SeparatorThickness, double PaneBorderHorizontal, double PaneBorderVertical,
        double? DividerPosition)
    {
        internal static bool TryCapture(LogicalBounds viewport, IReadOnlyList<StyleSheet> themes,
            IReadOnlyList<StyleSheet> authors, out MenuMetrics metrics)
        {
            metrics = default;
            if (viewport.Width <= 0 || viewport.Height <= 0 || !double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height))
                return false;

            var root = new UiRoot();
            try
            {
                root.AddClass("gubb-popup");
                root.AddClass("gubb-context-menu-popup");
                if (themes.Count > 0) root.AddClass("gubb-popup-themed");
                root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. themes]);
                root.SetStyleSheets(authors);
                var pane = new UiElement();
                pane.AddClass("gubb-context-menu-pane");
                pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
                pane.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                var viewportNode = new ScrollViewport();
                viewportNode.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                viewportNode.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
                var column = new UiElement();
                column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                var item = new Button("");
                item.SetFrameworkThemeFace(false);
                item.AddClass("menu-item");
                item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                item.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                item.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
                item.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
                item.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
                item.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
                item.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
                var separator = new MenuSeparatorControl();
                separator.AddClass("menu-separator");
                separator.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                separator.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
                separator.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
                separator.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
                separator.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
                separator.LocalStyle.Set(LayoutProperties.MarginBottom, 0d);
                separator.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
                separator.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
                column.AddChild(item);
                column.AddChild(separator);
                var scrollbar = new ScrollBar(viewportNode);
                scrollbar.AddClass("gubb-popup-scrollbar");
                pane.AddChild(viewportNode);
                pane.AddChild(scrollbar);
                viewportNode.AddChild(column);
                root.AddChild(pane);
                _ = new StyleResolver().Update(root, viewport.Width, viewport.Height);

                if (HasMetricDiagnostic(root, pane, "width", "padding", "padding-top", "padding-right", "padding-bottom", "padding-left",
                        "border", "border-width", "border-left-width", "border-right-width", "border-top-width", "border-bottom-width") ||
                    HasMetricDiagnostic(root, item, "height", "margin", "margin-bottom") ||
                    HasMetricDiagnostic(root, scrollbar, "width") ||
                    HasMetricDiagnostic(root, separator, "height", "padding", "padding-left", "padding-right", "border", "border-width", "border-top", "border-top-width") ||
                    !TryPixels(pane, LayoutProperties.Width, out double preferredPaneWidth) ||
                    !TryPixels(item, LayoutProperties.Height, out double buttonFaceHeight) ||
                    !TryNonNegative(item, LayoutProperties.MarginBottom, out double itemGap) ||
                    !PopupInsets.TryRead(pane, out PopupInsets panePadding) ||
                    !TryPixels(scrollbar, LayoutProperties.Width, out double scrollbarWidth, allowZero: true) ||
                    !TryNonNegative(separator, LayoutProperties.PaddingLeft, out double separatorLeftInset) ||
                    !TryNonNegative(separator, LayoutProperties.PaddingRight, out double separatorRightInset) ||
                    !TryPixels(separator, LayoutProperties.BorderTopWidth, out double separatorThickness, allowZero: true)) return false;
                if (!TrySeparatorHeight(separator, out double? authoredSeparatorHeight)) return false;
                double? dividerPosition = null;
                if (separator.TryGetEffectiveStyle(StyleProperties.ChoiceFarEdgeColor,
                        out EffectiveStyle<RgbColor?> separatorGutter) && separatorGutter.Value.HasValue)
                {
                    if (!TryNonNegative(item, StyleProperties.IconSlotWidth, out double iconSlotWidth)) return false;
                    dividerPosition = OrdinaryRowHorizontalInset + iconSlotWidth;
                }
                double rowStride = buttonFaceHeight + itemGap;
                (double paneBorderHorizontal, double paneBorderVertical) = BlockLayout.BorderExtents(pane);
                if (!double.IsFinite(rowStride) || rowStride < buttonFaceHeight ||
                    !double.IsFinite(paneBorderHorizontal) || !double.IsFinite(paneBorderVertical) ||
                    panePadding.Horizontal + paneBorderHorizontal >= preferredPaneWidth ||
                    !double.IsFinite(rowStride + panePadding.Vertical + paneBorderVertical)) return false;
                double separatorHeight = authoredSeparatorHeight ?? rowStride;
                metrics = new(rowStride, buttonFaceHeight, panePadding, preferredPaneWidth, scrollbarWidth,
                    separatorLeftInset, separatorRightInset, separatorHeight, separatorThickness, paneBorderHorizontal,
                    paneBorderVertical, dividerPosition);
                return true;
            }
            finally { root.Dispose(); }
        }

        private static bool TryPixels(UiElement element, StyleProperty<LayoutLength> property, out double value, bool allowZero = false)
        {
            value = 0;
            if (!element.TryGetEffectiveStyle(property, out EffectiveStyle<LayoutLength> style)) return false;
            LayoutLength length = style.Value;
            value = length.Value;
            return length.Kind == LayoutLengthKind.Pixels && double.IsFinite(value) && (allowZero ? value >= 0 : value > 0);
        }

        private static bool TryNonNegative(UiElement element, StyleProperty<double> property, out double value)
        {
            value = 0;
            return element.TryGetEffectiveStyle(property, out EffectiveStyle<double> style) &&
                (value = style.Value) >= 0 && double.IsFinite(value);
        }

        private static bool TrySeparatorHeight(UiElement separator, out double? height)
        {
            height = null;
            if (!separator.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> style)) return false;
            if (style.Value.Kind == LayoutLengthKind.Auto) return true;

            double value = style.Value.Value;
            if (style.Value.Kind != LayoutLengthKind.Pixels || value < 0 || !double.IsFinite(value)) return false;
            height = value;
            return true;
        }

        private static bool HasMetricDiagnostic(UiRoot root, UiElement element, params string[] properties) =>
            root.StyleDiagnosticsTruncated || root.StyleDiagnostics.Any(diagnostic =>
                ReferenceEquals(diagnostic.Element, element) && properties.Contains(diagnostic.PropertyName, StringComparer.Ordinal));
    }

    private sealed class MenuSeparatorControl : Control
    {
        private readonly MenuMetrics? _metrics;
        internal MenuSeparatorControl(MenuMetrics? metrics = null) { _metrics = metrics; IsTabStop = false; }

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth) => new(0, 0, 0);

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> color)
                ? color.Value : FrameworkStyleDefaults.Foreground;
            MenuMetrics metrics = _metrics ?? default;
            RgbColor? gutterColour = TryGetEffectiveStyle(StyleProperties.ChoiceFarEdgeColor,
                out EffectiveStyle<RgbColor?> gutterStyle) ? gutterStyle.Value : null;
            double? dividerPosition = null;
            if (metrics.DividerPosition is { } panePosition &&
                TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> padding))
                dividerPosition = panePosition - padding.Value;
            return new MenuSeparatorDrawing(foreground, metrics.SeparatorThickness, gutterColour, dividerPosition);
        }
    }

    private sealed class MenuItemControl(string caption, bool isSubmenu) : Button(caption)
    {
        internal double? DividerPosition { get; set; }

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth) =>
            MeasureContentCore(context, availableWidth, artworkReplacesCaption: !isSubmenu);

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            var button = (ButtonDrawing)CaptureDrawingCore(context, captureChoiceArtwork: false);
            bool hasCheckArtwork = TryGetEffectiveStyle(StyleProperties.ChoiceMarkImage,
                out EffectiveStyle<IconImage?> markImage) && markImage.Value is not null &&
                markImage.Source.Origin != StyleOrigin.Initial;
            ChoiceArtworkState? choiceArtwork = button.CheckState.HasValue || hasCheckArtwork
                ? DrawingStyleCapture.CaptureChoiceArtwork(this, explicitChoiceGeometry: false,
                    markImageUsesForeground: hasCheckArtwork)
                : null;
            CapturedIcon? submenuArtwork = isSubmenu && button.UsesButtonArtwork
                ? button.ButtonArtworkImage
                : null;
            ButtonDrawing textButton = isSubmenu ? button with { UsesButtonArtwork = false } : button;
            return new MenuItemDrawing(textButton, hasCheckArtwork, isSubmenu, DividerPosition,
                choiceArtwork, submenuArtwork);
        }
    }

    internal sealed record MenuItemDrawing(ButtonDrawing Button, bool HasCheckArtwork, bool IsSubmenu,
        double? DividerPosition, ChoiceArtworkState? ChoiceArtwork, CapturedIcon? SubmenuArtwork) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            if (Button.BackgroundColor is { } background)
                context.FillRectangle(new LogicalBounds(0, 0, width, height), background);

            double checkSlotWidth = HasCheckArtwork
                ? Button.IconSlotWidth
                : Button.CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(width) : 0;
            LogicalBounds markerBounds = HasCheckArtwork
                ? CheckMarkerGeometry.Bounds(new LogicalBounds(0, 0, DividerPosition ?? checkSlotWidth, height))
                : Button.CheckState.HasValue ? CheckMarkerGeometry.Bounds(new LogicalBounds(0, 0, width, height)) : default;
            if (HasCheckArtwork && ChoiceArtwork is { FarEdge: { } gutterColour } &&
                DividerPosition is { } dividerPosition && dividerPosition > 0 && dividerPosition < width)
                context.FillRectangle(new LogicalBounds(dividerPosition, 0, 1, height), gutterColour);

            if (Button.CheckState is { } checkedValue)
            {
                if (HasCheckArtwork)
                {
                    if (checkedValue && ChoiceArtwork is { HasMarkImage: true, MarkImage: { } mark } &&
                        context.SupportsRasterImages)
                    {
                        double extent = Math.Min(Button.IconSlotHeight, Math.Min(markerBounds.Width, markerBounds.Height));
                        if (extent > 0)
                        {
                            double x = markerBounds.X + (markerBounds.Width - extent) / 2;
                            double y = markerBounds.Y + (markerBounds.Height - extent) / 2;
                            context.DrawImage(mark, LabelDrawingGeometry.FitIcon(mark, x, y, extent));
                        }
                    }
                }
                else
                {
                    new CheckBoxDrawing(checkedValue, false, false, Button.Foreground,
                        new RgbaColor(80, 160, 220, byte.MaxValue), null, ChoiceArtwork)
                        .DrawAt(context, markerBounds);
                }
            }

            double textGap = HasCheckArtwork ? DividerPosition.HasValue ? 6 : 3 : 0;
            double captionLeft = checkSlotWidth + textGap;
            double trailingWidth = IsSubmenu ? 16 : 0;
            LogicalBounds captionBounds = new(captionLeft, 0,
                Math.Max(0, width - captionLeft - trailingWidth), height);
            Button.DrawCaption(context, captionBounds, Button.Alignment, verticalCenter: true);

            if (IsSubmenu)
            {
                double extent = Math.Min(16, Math.Max(0, height));
                double x = Math.Max(0, width - extent);
                double y = (height - extent) / 2;
                if (SubmenuArtwork is { } artwork && context.SupportsRasterImages)
                    context.DrawImage(artwork, LabelDrawingGeometry.FitIcon(artwork, x, y, extent));
                else
                    context.DrawText("›", Button.FontFamily, Button.FontSize, Button.Foreground,
                        new LogicalBounds(x, y, extent, extent), alignment: TextAlignment.Center,
                        fontWeight: Button.Weight, verticalCenter: true, spacing: Button.Spacing);
            }
        }

    }

    private sealed record MenuSeparatorDrawing(RgbaColor Foreground, double Thickness, RgbColor? GutterColour,
        double? DividerPosition) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            double lineLeft = GutterColour.HasValue && DividerPosition.HasValue
                ? Math.Clamp(DividerPosition.Value + 1, 0, width)
                : 0;
            context.FillRectangle(new LogicalBounds(lineLeft, Math.Max(0, (height - Thickness) / 2),
                Math.Max(0, width - lineLeft), Thickness), Foreground);

            if (GutterColour is { } gutterColour && DividerPosition is { } dividerPosition &&
                dividerPosition > 0 && dividerPosition < width)
                context.FillRectangle(new LogicalBounds(dividerPosition, 0, 1, height), gutterColour);
        }
    }

    private MenuAction[] _actions = [];
    private readonly Func<(UiElement? Control, long AttachmentVersion), MenuAction[]> _actionSupplier;
    private readonly Func<IReadOnlyList<StyleSheet>?> _themeSupplier;
    private readonly Func<IReadOnlyList<StyleSheet>?> _authorSupplier;
    private readonly Action _changed;
    private readonly PlainTextPreparer? _prepareText;
    private readonly TextContentMeasurer? _measureText;
    private readonly UiElement _target;
    private readonly bool _menuBarHeader;
    private readonly bool _tabContinuesFocus;
    private readonly long _targetRegistrationId;
    internal Func<bool>? IsOpeningSourceCurrent { get; set; }
    internal Action? RetireOpening { get; set; }
    private UiRoot? _root;
    private ControlCoordinator? _controls;
    private ScrollViewport? _viewport;
    private UiElement? _column;
    private ScrollBar? _scrollBar;
    private Control[] _buttons = [];
    private UiRoot? _childRoot;
    private ControlCoordinator? _childControls;
    private long _childGeneration;
    private int _childOpenerIndex = -1;
    private ScrollViewport? _childViewport;
    private UiElement? _childColumn;
    private ScrollBar? _childScrollBar;
    private Control[] _childButtons = [];
    private MenuAction[] _childActions = [];
    private LogicalBounds _childBounds;
    private int _childSelected = -1;
    private int _childPendingPointerAction = -1;
    private ControlCoordinator? _pressedPane;
    private MenuPointerButton? _pressedButton;
    private int _selected = -1;
    private long _selectionRevision;
    private int _pendingPointerAction = -1;
    private IReadOnlyList<StyleSheet> _themeSnapshot;
    private IReadOnlyList<StyleSheet> _authorSnapshot;
    private MenuMetrics? _menuMetrics;
    private bool _busy;
    private bool _opening;
    private bool _openingActivationCompleted;
    private bool _openingPointerFocusCaptured;
    private bool _cancelRequested;
    private bool _disposed;
    private ControlCoordinator? _mainCoordinator;
    private MenuOperationContext? _operation;
    private ControlCoordinator.MenuSuspension? _suspension;
    internal ControlCoordinator.MenuInputState LastDismissedState { get; private set; }
    private long _targetAttachment;
    private long _sessionVersion;
    private long _geometryRevision;
    private long _openingFocusRevision;
    private long _openingInputRevision;
    private long _openingInteractionGeneration;
    private LogicalBounds _targetBoundsSnapshot;
    private LogicalBounds _targetClipSnapshot;
    private LogicalBounds _placementBounds;
    private (UiElement? Control, long AttachmentVersion) _savedFocus;
    private readonly HashSet<MenuPointerButton> _consumedReleases = [];
    private ControlCoordinator? _lastPointerCoordinator;
    private sealed record TestingRowReceipt(ContextMenuSession Owner, long SessionVersion, long OperationSerial, long RegistrationId,
        long TargetAttachment, int Level, int Index, ControlCoordinator Controls, Control Row, MenuAction Action,
        long PaneGeneration, int PaneOpenerIndex, long ChildGeneration, int? ChildOpenerIndex,
        bool HasOpenSubmenu, LogicalBounds PaneBounds, LogicalBounds? ChildBounds,
        LogicalBounds Bounds, LogicalBounds Clip, long RowAttachment);

    internal LogicalBounds Bounds { get; private set; }
    internal ControlCoordinator? Controls => _controls;
    internal ControlCoordinator? ChildControls => _childControls;
    internal bool IsOpen => _controls is not null && !_busy;
    internal bool HasOpenSubmenu => _childControls is not null;

    internal void SetInputCueModality(bool show)
    {
        _mainCoordinator?.SetShowFocusCues(show && _childControls is null);
        _controls?.SetShowFocusCues(show && _childControls is null);
        _childControls?.SetShowFocusCues(show);
    }
    internal bool IsTestingSnapshotReady => IsOpen && _controls?.HasCompletedObservationLayout == true &&
        (_childControls is null || _childControls.HasCompletedObservationLayout);
    internal bool IsModal => _controls is not null || _busy;
    internal bool IsTransitioning => _busy;
    internal bool IsEnabledSubmenuSelected => !_busy && _childControls is null && _controls is not null &&
        (uint)_selected < (uint)_actions.Length && _actions[_selected].Enabled && _actions[_selected].IsSubmenu;
    internal bool IsOpening => _busy && _opening;
    internal UiElement Target => _target;
    internal long TargetRegistrationId => _targetRegistrationId;
    internal long TargetAttachment => _targetAttachment;
    internal long GeometryRevision => _geometryRevision;
    internal long SessionVersion => _sessionVersion;
    internal (UiElement? Control, long AttachmentVersion) SavedFocus => _savedFocus;
    internal long OperationSerial => _suspension?.OperationSerial ?? 0;
    internal ControlCoordinator.MenuSuspension? Suspension => _suspension;
    internal (double X, double Y)? ReadTestingObservedPointer()
    {
        ControlCoordinator? controls = _lastPointerCoordinator;
        return controls is null || (!ReferenceEquals(controls, _controls) && !ReferenceEquals(controls, _childControls))
            ? null : controls.ObservedPointer;
    }

    internal bool OwnsTestingMenuHit(object receipt, double x, double y)
    {
        if (receipt is not TestingRowReceipt row || !IsTestingReceiptCurrent(row, out _, validateHost: false) ||
            row.Level == 0 && row.ChildBounds is { } childBounds && childBounds.Contains(x, y)) return false;
        bool hitOwned = row.Controls.TryGetActualHitPlacement(x, y, out Control? hit,
            out LogicalBounds hitBounds, out LogicalBounds hitClip, out _, completedLayoutOnly: true) &&
            ReferenceEquals(hit, row.Row) && hitBounds == row.Bounds && hitClip == row.Clip;
        return hitOwned && IsTestingReceiptCurrent(row, out _, validateHost: false);
    }

    internal bool IsTargetPlacementCurrent(ControlCoordinator coordinator) =>
        TryGetTargetPlacement(coordinator, out LogicalBounds bounds, out LogicalBounds clip) &&
        bounds == _targetBoundsSnapshot && clip == _targetClipSnapshot;

    private bool TryGetTargetPlacement(ControlCoordinator coordinator, out LogicalBounds bounds, out LogicalBounds clip)
    {
        if (_target is Control control)
            return coordinator.TryGetDisplayPlacement(control, out bounds, out clip);

        if (!coordinator.TryGetDisplayPlacement(_target, out bounds, out clip) || _target.IsDisposed || !_target.IsInputEligible)
        {
            bounds = clip = default;
            return false;
        }
        return true;
    }

    internal bool TryGetTestingSnapshot(out PopupMenuTestingSnapshot? snapshot)
    {
        snapshot = null;
        if (_disposed || _busy || !IsTestingSnapshotReady || _controls is null) return false;
        long sessionVersion = _sessionVersion;
        long operationSerial = OperationSerial;
        long registrationId = _targetRegistrationId;
        long targetAttachment = _targetAttachment;
        long childGeneration = _childGeneration;
        int? childOpener = _childControls is null ? null : _childOpenerIndex;
        bool hasChild = _childControls is not null;
        LogicalBounds? childBounds = hasChild ? _childBounds : null;
        ControlCoordinator controls = _controls;
        PopupMenuTestingRow[] rows = EnumerateTestingRows().ToArray();
        if (_disposed || _busy || !IsTestingSnapshotReady || !ReferenceEquals(_controls, controls) ||
            _sessionVersion != sessionVersion || OperationSerial != operationSerial || _targetRegistrationId != registrationId ||
            _targetAttachment != targetAttachment || _target.IsDisposed || _target.AttachmentVersion != targetAttachment ||
            _childGeneration != childGeneration ||
            (_childControls is not null) != hasChild || (hasChild && (_childOpenerIndex != childOpener || _childBounds != childBounds)))
            return false;
        snapshot = new(sessionVersion, operationSerial, _targetRegistrationId, _targetAttachment,
            hasChild, childGeneration, childOpener, childBounds, Array.AsReadOnly(rows));
        return true;
    }

    private IEnumerable<PopupMenuTestingRow> EnumerateTestingRows()
    {
        if (_controls is not { } controls) yield break;
        for (int index = 0; index < Math.Min(_buttons.Length, _actions.Length); index++)
            if (TryCreateTestingRow(controls, _buttons, _actions, Bounds, 0, _selected, _sessionVersion, -1,
                    index, out PopupMenuTestingRow? row) && IsTestingRowVisible(row!)) yield return row!;
        if (_childControls is not { } childControls) yield break;
        for (int index = 0; index < Math.Min(_childButtons.Length, _childActions.Length); index++)
            if (TryCreateTestingRow(childControls, _childButtons, _childActions, _childBounds, 1, _childSelected,
                    _childGeneration, _childOpenerIndex, index, out PopupMenuTestingRow? row) && IsTestingRowVisible(row!)) yield return row!;
    }

    private static bool IsTestingRowVisible(PopupMenuTestingRow row)
    {
        LogicalBounds visible = row.Bounds.Intersect(row.Clip).Intersect(row.PaneBounds);
        return visible.Width > 0 && visible.Height > 0;
    }

    private bool TryCreateTestingRow(ControlCoordinator controls, Control[] buttons, MenuAction[] actions,
        LogicalBounds pane, int level, int selected, long paneGeneration, int paneOpenerIndex, int index,
        out PopupMenuTestingRow? observation)
    {
        observation = null;
        if (!controls.TryGetDisplayPlacement(buttons[index], out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false)) return false;
        LogicalBounds visible = bounds.Intersect(clip).Intersect(pane);
        MenuAction action = actions[index];
        var receipt = new TestingRowReceipt(this, _sessionVersion, OperationSerial, _targetRegistrationId,
            _targetAttachment, level, index, controls, buttons[index], action, paneGeneration, paneOpenerIndex,
            _childGeneration, _childControls is null ? null : _childOpenerIndex, _childControls is not null,
            pane, _childControls is null ? null : _childBounds, bounds, clip, buttons[index].AttachmentVersion);
        PopupTestingMenuRowKind kind = action.IsSeparator ? PopupTestingMenuRowKind.Separator :
            action.IsSubmenu ? PopupTestingMenuRowKind.Submenu : PopupTestingMenuRowKind.Action;
        observation = new(index, level, action.Label, kind,
            action.Enabled, action.IsChecked, index == selected, action.Children is { Length: > 0 }, bounds, clip, pane,
            _childControls is null ? null : _childBounds, paneGeneration, paneOpenerIndex, receipt);
        return true;
    }

    internal bool TryGetTestingMenuRow(PopupMenuTestingTarget target, out PopupMenuTestingRow? row,
        out PopupTestingFailure failure)
    {
        row = null;
        failure = PopupTestingFailure.None;
        if (!IsTestingSnapshotReady || _target.IsDisposed || _target.AttachmentVersion != _targetAttachment ||
            target.SessionVersion != _sessionVersion ||
            target.OperationSerial != OperationSerial || target.RegistrationId != _targetRegistrationId ||
            target.Attachment != _targetAttachment)
        { failure = PopupTestingFailure.SessionChanged; return false; }
        if (target.ChildGeneration != _childGeneration || target.ChildOpenerIndex != (_childControls is null ? null : _childOpenerIndex) ||
            target.HasOpenSubmenu != (_childControls is not null))
        { failure = PopupTestingFailure.PaneChanged; return false; }
        ControlCoordinator? controls;
        Control[] buttons;
        MenuAction[] actions;
        LogicalBounds pane;
        long generation;
        int opener;
        int selected;
        if (target.Level == 0)
        {
            controls = _controls; buttons = _buttons; actions = _actions; pane = Bounds;
            generation = _sessionVersion; opener = -1; selected = _selected;
        }
        else if (target.Level == 1)
        {
            controls = _childControls; buttons = _childButtons; actions = _childActions; pane = _childBounds;
            generation = _childGeneration; opener = _childOpenerIndex; selected = _childSelected;
        }
        else
        { failure = PopupTestingFailure.UnsupportedPaneLevel; return false; }
        if (controls is null || target.PaneGeneration != generation || target.PaneOpenerIndex != opener ||
            (uint)target.Index >= (uint)Math.Min(buttons.Length, actions.Length))
        { failure = PopupTestingFailure.PaneChanged; return false; }
        if (!ReferenceEquals(controls, target.Level == 0 ? _controls : _childControls))
        { failure = PopupTestingFailure.RouteChanged; return false; }
        if (!TryCreateTestingRow(controls, buttons, actions, pane, target.Level, selected, generation, opener,
                target.Index, out row))
        { failure = PopupTestingFailure.PlacementMissing; return false; }
        if (row!.Receipt is not TestingRowReceipt receipt || !IsTestingReceiptCurrent(receipt, out failure) ||
            !IsTestingReceiptCurrent(receipt, out failure, validateHost: false))
        { row = null; return false; }
        return true;
    }

    internal PopupMenuTestingActionFacts ObserveTestingMenuAction(object receipt, double x, double y)
    {
        if (receipt is not TestingRowReceipt row || !IsTestingReceiptCurrent(row, out _))
            return new(false, false, false, false, PopupTestingObservedPane.None);
        bool childOccluded = row.Level == 0 && row.ChildBounds is { } childBounds && childBounds.Contains(x, y);
        bool hitOwned = !childOccluded && row.Controls.TryGetActualHitPlacement(x, y, out Control? hit,
            out LogicalBounds hitBounds, out LogicalBounds hitClip, out _, completedLayoutOnly: true) &&
            ReferenceEquals(hit, row.Row) && hitBounds == row.Bounds && hitClip == row.Clip;
        bool hostCurrent = _operation is { } operation && IsHostCurrent(operation);
        PopupTestingObservedPane observedPane = PopupTestingObservedPane.None;
        ControlCoordinator? observedCoordinator = _lastPointerCoordinator;
        if (observedCoordinator is not null &&
            (ReferenceEquals(observedCoordinator, _controls) || ReferenceEquals(observedCoordinator, _childControls)))
        {
            (double X, double Y)? observed = observedCoordinator.ObservedPointer;
            if (observed is { } point && point.X == x && point.Y == y)
            {
                ControlCoordinator expected = row.Controls;
                observedPane = ReferenceEquals(observedCoordinator, expected)
                    ? PopupTestingObservedPane.Expected : PopupTestingObservedPane.Other;
            }
        }
        bool stillCurrent = IsTestingReceiptCurrent(row, out _, validateHost: false);
        return new(stillCurrent, hitOwned && stillCurrent, childOccluded, hostCurrent && stillCurrent,
            stillCurrent ? observedPane : PopupTestingObservedPane.None);
    }

    private bool IsTestingReceiptCurrent(TestingRowReceipt receipt, out PopupTestingFailure failure,
        bool validateHost = true)
    {
        failure = PopupTestingFailure.None;
        if (!ReferenceEquals(receipt.Owner, this) || _disposed || _busy || !IsOpen || !IsTestingSnapshotReady ||
            receipt.SessionVersion != _sessionVersion ||
            receipt.OperationSerial != OperationSerial || receipt.RegistrationId != _targetRegistrationId ||
            receipt.TargetAttachment != _targetAttachment)
        { failure = PopupTestingFailure.SessionChanged; return false; }
        if (receipt.ChildGeneration != _childGeneration || receipt.ChildOpenerIndex != (_childControls is null ? null : _childOpenerIndex) ||
            receipt.HasOpenSubmenu != (_childControls is not null) || receipt.ChildBounds != (_childControls is null ? null : _childBounds))
        { failure = PopupTestingFailure.PaneChanged; return false; }
        ControlCoordinator? controls = receipt.Level == 0 ? _controls : receipt.Level == 1 ? _childControls : null;
        Control[] buttons = receipt.Level == 0 ? _buttons : _childButtons;
        MenuAction[] actions = receipt.Level == 0 ? _actions : _childActions;
        LogicalBounds pane = receipt.Level == 0 ? Bounds : _childBounds;
        long generation = receipt.Level == 0 ? _sessionVersion : _childGeneration;
        int opener = receipt.Level == 0 ? -1 : _childOpenerIndex;
        if (controls is null || !ReferenceEquals(controls, receipt.Controls) || receipt.PaneGeneration != generation ||
            receipt.PaneOpenerIndex != opener || receipt.PaneBounds != pane ||
            (uint)receipt.Index >= (uint)Math.Min(buttons.Length, actions.Length))
        { failure = PopupTestingFailure.PaneChanged; return false; }
        if (!ReferenceEquals(buttons[receipt.Index], receipt.Row) || !ReferenceEquals(actions[receipt.Index], receipt.Action) ||
            receipt.Row.IsDisposed || receipt.Row.IsDetaching || receipt.Row.AttachmentVersion != receipt.RowAttachment)
        { failure = PopupTestingFailure.RowChanged; return false; }
        if (_operation is not { } operation || validateHost && !IsHostCurrent(operation) || _target.IsDisposed ||
            _target.AttachmentVersion != _targetAttachment)
        { failure = PopupTestingFailure.RouteChanged; return false; }
        if (!controls.TryGetDisplayPlacement(receipt.Row, out LogicalBounds bounds, out LogicalBounds clip,
                completedLayoutOnly: true, requireEnabled: false))
        { failure = PopupTestingFailure.PlacementMissing; return false; }
        if (bounds != receipt.Bounds || clip != receipt.Clip)
        { failure = PopupTestingFailure.GeometryChanged; return false; }
        return true;
    }

    internal void SetSavedFocus(UiElement? control, long attachmentVersion)
    {
        if (_disposed || _busy || _controls is null) return;
        _savedFocus = (control, attachmentVersion);
    }

    internal MenuOpenResult TryOpen(MenuOperationContext context)
    {
        if (_disposed) return MenuOpenResult.Unavailable;
        if (_busy || _controls is not null || _consumedReleases.Count > 0) return MenuOpenResult.Busy;
        _busy = true;
        _opening = true;
        _openingActivationCompleted = false;
        _sessionVersion++;
        _cancelRequested = false;
        _operation = context;
        _mainCoordinator = context.MainCoordinator;
        bool showFocusCues = _menuBarHeader
            ? context.MainCoordinator.ShowFocusCues
            : context.Invocation == MenuInvocation.Keyboard;
        long openingAttachment = _target.AttachmentVersion;
        _targetAttachment = openingAttachment;
        _geometryRevision = context.GeometryRevision;
        bool opened = false;
        bool ActivationIsCurrent() => context.ValidateOpeningActivation?.Invoke() ?? true;
        bool ActivationAndPointerFocusAreCurrent() => ActivationIsCurrent() && IsOpeningPointerFocusCurrent(context);
        try
        {
            context.MainCoordinator.SetShowFocusCues(showFocusCues);
            if (_disposed || !ReferenceEquals(_operation, context)) return MenuOpenResult.Unavailable;
            var savedFocus = context.Invocation == MenuInvocation.Pointer
                ? context.MainCoordinator.CaptureKeyboardFocus()
                : default;
            if (context.Invocation == MenuInvocation.Pointer)
            {
                _openingFocusRevision = savedFocus.FocusRevision;
                _openingInputRevision = savedFocus.InputRevision;
                _openingInteractionGeneration = context.MainCoordinator.InteractionGeneration;
                _openingPointerFocusCaptured = true;
                _savedFocus = (savedFocus.Control, savedFocus.AttachmentVersion);
            }
            if (!context.GeometryKnown || context.ContentBounds.Width <= 0 || context.ContentBounds.Height <= 0 ||
                !IsCurrent(context, requireFocus: false, requireTargetPlacement: false) || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            OverlayHostFacts facts = context.ReadHostFacts();
            if (facts.NativeGestureActive || facts.NativeInputBlocked) return MenuOpenResult.Unavailable;

            context.UpdateMainLayout();
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: false) || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            if (context.MainCoordinator.HasInputInteraction || context.ReadHostFacts().NativeInputBlocked)
                return MenuOpenResult.Unavailable;
            if (_target.IsDisposed || _target.AttachmentVersion != openingAttachment ||
                _menuBarHeader && (_target is not Button header || !context.MainCoordinator.IsMenuBarHeaderEligible(header)))
                return MenuOpenResult.InvalidTarget;
            bool hasPlacement = TryGetTargetPlacement(context.MainCoordinator, out LogicalBounds targetBounds, out LogicalBounds targetClip);
            if (!IsOpeningPointerFocusCurrent(context)) return MenuOpenResult.Unavailable;
            if (!hasPlacement) return MenuOpenResult.InvalidTarget;
            _targetBoundsSnapshot = targetBounds;
            _targetClipSnapshot = targetClip;

            if (context.Invocation == MenuInvocation.Keyboard)
            {
                savedFocus = context.MainCoordinator.CaptureKeyboardFocus();
                _openingFocusRevision = savedFocus.FocusRevision;
                _openingInputRevision = savedFocus.InputRevision;
                _openingInteractionGeneration = context.MainCoordinator.InteractionGeneration;
            }
            _savedFocus = (savedFocus.Control, savedFocus.AttachmentVersion);
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: false)) return MenuOpenResult.Unavailable;
            facts = context.ReadHostFacts();
            LogicalBounds? capturedAnchorBounds = null;
            LogicalBounds? capturedAnchorClip = null;
            double x, y;
            if (context.Invocation == MenuInvocation.Keyboard)
            {
                if (!facts.KeyboardFocused || !(context.ValidateOpeningFocus?.Invoke(savedFocus.Control, savedFocus.AttachmentVersion) ??
                    ReferenceEquals(savedFocus.Control, _target))) return MenuOpenResult.InvalidTarget;
                x = Math.Max(targetBounds.X, targetClip.X);
                y = Math.Min(targetBounds.Bottom, targetClip.Bottom);
            }
            else
            {
                x = context.PointerX;
                y = context.PointerY;
                if (!double.IsFinite(x) || !double.IsFinite(y) || !context.ContentBounds.Contains(x, y) ||
                    !targetBounds.Contains(x, y) || !targetClip.Contains(x, y)) return MenuOpenResult.InvalidTarget;
            }
            if (context.PlacementAnchor is { } placementAnchor)
            {
                if (placementAnchor.IsDisposed || !IsSelfOrDescendantOf(placementAnchor, _target) ||
                    !context.MainCoordinator.TryGetDisplayPlacement(placementAnchor,
                        out LogicalBounds anchorBounds, out LogicalBounds anchorClip, completedLayoutOnly: true))
                    return MenuOpenResult.InvalidTarget;
                capturedAnchorBounds = anchorBounds;
                capturedAnchorClip = anchorClip;
                double left = Math.Max(anchorBounds.X, anchorClip.X);
                double top = Math.Max(anchorBounds.Y, anchorClip.Y);
                double right = Math.Min(anchorBounds.Right, anchorClip.Right);
                double bottom = Math.Min(anchorBounds.Bottom, anchorClip.Bottom);
                if (right <= left || bottom <= top) return MenuOpenResult.InvalidTarget;
                x = left + (right - left) / 2;
                y = bottom;
            }

            bool PlacementAnchorCurrent()
            {
                if (context.PlacementAnchor is not { } anchor) return true;
                return !anchor.IsDisposed && IsSelfOrDescendantOf(anchor, _target) &&
                    context.MainCoordinator.TryGetDisplayPlacement(anchor, out LogicalBounds currentBounds,
                        out LogicalBounds currentClip, completedLayoutOnly: true) &&
                    currentBounds == capturedAnchorBounds && currentClip == capturedAnchorClip;
            }

            _actions = _actionSupplier(_savedFocus);
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) ||
                !ActivationAndPointerFocusAreCurrent() || !PlacementAnchorCurrent())
                return MenuOpenResult.Unavailable;
            _themeSnapshot = _themeSupplier()?.ToArray() ?? [];
            _authorSnapshot = _authorSupplier()?.ToArray() ?? [];
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) ||
                !ActivationAndPointerFocusAreCurrent() || !PlacementAnchorCurrent())
                return MenuOpenResult.Unavailable;
            if (_actions.Length == 0) return MenuOpenResult.NoItems;
            LogicalBounds placementBounds = context.ContentBounds;
            if (context.ResolvePlacementBounds is { } resolvePlacement)
            {
                if (resolvePlacement(context.ContentBounds) is not { } resolvedPlacement) return MenuOpenResult.Unavailable;
                placementBounds = resolvedPlacement;
            }
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) ||
                !ActivationAndPointerFocusAreCurrent() || !PlacementAnchorCurrent()) return MenuOpenResult.Unavailable;
            if (placementBounds.Width <= 0 || placementBounds.Height < 0) return MenuOpenResult.InsufficientRoom;
            _placementBounds = placementBounds;
            if (!Open(context.ContentBounds, placementBounds, x, y)) return MenuOpenResult.InsufficientRoom;
            if (!IsCurrent(context, requireFocus: context.Invocation == MenuInvocation.Keyboard, requireTargetPlacement: true) ||
                !ActivationAndPointerFocusAreCurrent() || !PlacementAnchorCurrent()) return MenuOpenResult.Unavailable;

            ControlCoordinator.MenuInputState expected = context.MainCoordinator.CaptureMenuInputState();
            if (expected.OperationSerial != context.OperationSerial || !ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            _suspension = new ControlCoordinator.MenuSuspension(context.MainCoordinator, expected, context.OperationSerial);
            if (_target is Button targetButton)
            {
                if (context.RetireInvalidMenuTarget is not { } retireInvalidTarget ||
                    !context.MainCoordinator.AssociateMenuSuspension(_suspension, targetButton, _targetRegistrationId,
                        retireInvalidTarget)) return MenuOpenResult.Unavailable;
            }
            if (!ActivationAndPointerFocusAreCurrent()) return MenuOpenResult.Unavailable;
            ControlCoordinator.MenuInputCompletion suspensionResult = context.MainCoordinator.TrySuspendMenuInput(
                expected, _suspension, preserveNumericDraft: true,
                registeredHeader: _menuBarHeader ? (Button)_target : null,
                registrationId: _menuBarHeader ? _targetRegistrationId : 0);
            if (suspensionResult != ControlCoordinator.MenuInputCompletion.Completed ||
                !context.MainCoordinator.IsMenuInputStateCurrent(_suspension.LastOwnedState) ||
                context.ValidateOpeningSuspension?.Invoke(_suspension) == false) return MenuOpenResult.Unavailable;
            _openingActivationCompleted = true;
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: true)) return MenuOpenResult.Unavailable;
            context.RequestRepaint();
            if (!IsCurrent(context, requireFocus: false, requireTargetPlacement: true) ||
                !context.MainCoordinator.IsMenuInputStateCurrent(_suspension.LastOwnedState) ||
                context.ValidateOpeningSuspension?.Invoke(_suspension) == false) return MenuOpenResult.Unavailable;
            opened = true;
            _busy = false;
            _opening = false;
            return MenuOpenResult.Opened;
        }
        finally
        {
            if (!opened)
            {
                try { RetireOverlay(); }
                finally
                {
                    try
                    {
                        if (!_cancelRequested && _suspension is { WasSuspended: true } receipt && IsCoordinatorCurrent(context))
                            context.MainCoordinator.TryResumeMenuInput(receipt, context.ReadHostFacts().KeyboardFocused, _savedFocus.Control,
                                _savedFocus.AttachmentVersion, out _);
                    }
                    finally
                    {
                        ClearActiveState();
                    }
                }
            }
        }
    }

    private static bool IsSelfOrDescendantOf(UiElement element, UiElement ancestor)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;

        return false;
    }

    internal bool Observe(MenuOperationContext context, Func<bool>? continuation = null)
    {
        if (_busy) return true;
        ControlCoordinator? overlayControls = _controls;
        if (overlayControls is null) return false;
        long sessionVersion = _sessionVersion;
        bool OwnsOverlay() => ReferenceEquals(_controls, overlayControls) && _sessionVersion == sessionVersion;
        _busy = true;
        _operation = context;
        bool keepOpen = false;
        bool Continue() => continuation?.Invoke() ?? true;
        try
        {
            context.UpdateMainLayout();
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            bool valid = context.GeometryKnown && context.GeometryRevision == _geometryRevision &&
                IsCurrent(context, requireFocus: false, requireTargetPlacement: true) &&
                (IsOpeningSourceCurrent?.Invoke() ?? true);
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            keepOpen = valid && UpdateOpenOverlay(context.ContentBounds, _placementBounds, overlayControls, sessionVersion,
                () => OwnsOverlay() && Continue());
            if (!OwnsOverlay()) return true;
            if (!Continue()) { keepOpen = true; return true; }
            return keepOpen;
        }
        finally
        {
            if (OwnsOverlay())
            {
                _busy = false;
                if (!keepOpen && ReferenceEquals(_controls, overlayControls) && _sessionVersion == sessionVersion)
                    Dismiss(context, restoreSavedControl: true, expectedSessionVersion: sessionVersion);
            }
        }
    }

    internal bool Dismiss(MenuOperationContext context, bool restoreSavedControl, Action? finalAction = null,
        long expectedSessionVersion = 0)
    {
        if (expectedSessionVersion != 0 && expectedSessionVersion != _sessionVersion) return false;
        if (_busy)
        {
            _cancelRequested = true;
            return false;
        }
        if (_controls is null) return false;
        _busy = true;
        _opening = false;
        ControlCoordinator? main = _mainCoordinator;
        ControlCoordinator? overlayControls = _controls;
        UiElement? target = _target;
        long attachment = _targetAttachment;
        long revision = _geometryRevision;
        (UiElement? Control, long AttachmentVersion) savedFocus = _savedFocus;
        bool invokeAction = false;
        bool completed = false;
        LastDismissedState = default;
        ControlCoordinator.MenuSuspension? suspension = _suspension;
        _pendingPointerAction = -1;
        _selected = -1;
        try
        {
            context.EndNativeOwnership();
            if (suspension is null || !ReferenceEquals(suspension.Coordinator, main) ||
                !main!.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            if (_busy && IsHostCurrent(context) && ReferenceEquals(_controls, overlayControls))
            {
                overlayControls?.CancelInputAndClearHover();
                _childControls?.CancelInputAndClearHover();
            }
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            RetireOverlay();
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            if (IsHostAlive(context)) context.UpdateMainLayout();
            if (!main.IsMenuInputStateCurrent(suspension.LastOwnedState)) return false;
            OverlayHostFacts facts = context.ReadHostFacts();
            if (!facts.HostAlive || !facts.MainCoordinatorCurrent || !ReferenceEquals(main, context.MainCoordinator)) return false;
            UiElement? restoreTarget = restoreSavedControl ? savedFocus.Control : null;
            long restoreAttachment = restoreSavedControl ? savedFocus.AttachmentVersion : 0;
            ControlCoordinator.MenuInputCompletion focusResult = main.TryResumeMenuInput(suspension,
                facts.KeyboardFocused, restoreTarget, restoreAttachment, out ControlCoordinator.MenuInputState completedState);
            completed = focusResult is ControlCoordinator.MenuInputCompletion.Completed or
                ControlCoordinator.MenuInputCompletion.CompletedWithoutTarget;
            if (!completed || !main.IsMenuInputStateCurrent(completedState)) return false;
            LastDismissedState = completedState;
            context.RequestRepaint();
            if (!main.IsMenuInputStateCurrent(completedState)) return false;

            if (finalAction is not null && main is not null && target is not null &&
                context.GeometryKnown && context.GeometryRevision == revision && IsHostCurrent(context))
            {
                facts = context.ReadHostFacts();
                invokeAction = facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent &&
                    facts.GeometryRevision == revision && ReferenceEquals(context.MainCoordinator, main) &&
                    !target.IsDisposed && target.AttachmentVersion == attachment &&
                    TryGetTargetPlacement(main, out _, out _) &&
                    !target.IsDisposed && target.AttachmentVersion == attachment &&
                    ReferenceEquals(_target, target) && ReferenceEquals(main, _mainCoordinator) &&
                    ReferenceEquals(context.MainCoordinator, main) && IsHostCurrent(context) &&
                    context.ReadHostFacts() is { HostAlive: true, AcceptingInput: true, MainCoordinatorCurrent: true } afterPlacement &&
                    afterPlacement.GeometryRevision == revision;
            }
            if (invokeAction)
            {
                context.ReleasePointerCapture();
                invokeAction = main!.IsMenuInputStateCurrent(completedState) && IsHostCurrent(context) &&
                    context.ReadHostFacts().AcceptingInput;
            }
        }
        finally
        {
            try { RetireOverlay(); }
            finally { ClearActiveState(); }
        }

        if (invokeAction && finalAction is not null)
        {
            finalAction();
            return true;
        }
        _suspension = null;
        return completed;
    }

    internal ControlCoordinator.MenuInputCompletion RetireForHeaderReconciliation(
        ControlCoordinator.MenuSuspension receipt, MenuOperationContext context, Func<bool>? ownershipCurrent = null)
    {
        ControlCoordinator? main = _mainCoordinator;
        if (main is null || !ReferenceEquals(context.MainCoordinator, main) || !ReferenceEquals(_suspension, receipt) ||
            !receipt.WasSuspended || !ReferenceEquals(receipt.Coordinator, main) ||
            !main.IsMenuInputStateCurrent(receipt.LastOwnedState))
            return ControlCoordinator.MenuInputCompletion.Superseded;

        bool opening = _opening;
        ControlCoordinator? overlayControls = _controls;
        UiRoot? overlayRoot = _root;
        ControlCoordinator? overlayChildControls = _childControls;
        UiRoot? overlayChildRoot = _childRoot;
        _cancelRequested = true;
        _sessionVersion++;
        long retirementVersion = _sessionVersion;
        _opening = false;
        _openingActivationCompleted = true;
        ReleaseMenuSnapshot();
        _selected = -1;
        _pendingPointerAction = -1;
        _consumedReleases.Clear();
        if (!opening)
        {
            _suspension = null;
            _operation = null;
            _mainCoordinator = null;
            _savedFocus = default;
            _targetAttachment = 0;
        }
        _busy = true;
        ControlCoordinator.MenuInputCompletion completion = ControlCoordinator.MenuInputCompletion.Superseded;
        Exception? failure = null;
        try
        {
            context.EndNativeOwnership();
            if (!main.IsMenuInputStateCurrent(receipt.LastOwnedState) || ownershipCurrent?.Invoke() == false)
                completion = ControlCoordinator.MenuInputCompletion.Superseded;
            else
            {
                context.ReleasePointerCapture();
                if (main.IsMenuInputStateCurrent(receipt.LastOwnedState) && ownershipCurrent?.Invoke() != false)
                    completion = ControlCoordinator.MenuInputCompletion.Completed;
            }
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            try { RetireOverlay(overlayControls, overlayRoot, overlayChildControls, overlayChildRoot); }
            catch (Exception cleanupException)
            {
                failure = failure is null ? cleanupException : new AggregateException(failure, cleanupException);
            }
            if (_sessionVersion == retirementVersion && ReferenceEquals(_controls, null) && ReferenceEquals(_root, null) &&
                ReferenceEquals(_childControls, null) && ReferenceEquals(_childRoot, null))
            {
                if (!opening) ClearOwnership();
                _busy = false;
                _opening = false;
                _cancelRequested = true;
            }
        }
        if (failure is null && completion == ControlCoordinator.MenuInputCompletion.Completed &&
            (!main.IsMenuInputStateCurrent(receipt.LastOwnedState) || ownershipCurrent?.Invoke() == false))
            completion = ControlCoordinator.MenuInputCompletion.Superseded;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return completion;
    }

    private bool IsHostAlive(MenuOperationContext context)
    {
        OverlayHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.AcceptingInput && facts.MainCoordinatorCurrent && ReferenceEquals(context.MainCoordinator, _mainCoordinator);
    }

    private bool IsCoordinatorCurrent(MenuOperationContext context)
    {
        OverlayHostFacts facts = context.ReadHostFacts();
        return facts.HostAlive && facts.MainCoordinatorCurrent && ReferenceEquals(context.MainCoordinator, _mainCoordinator);
    }

    private bool IsHostCurrent(MenuOperationContext context) => !_disposed && !_cancelRequested && IsHostAlive(context) &&
        context.ReadHostFacts().GeometryRevision == context.GeometryRevision;

    private bool IsCurrent(MenuOperationContext context, bool requireFocus, bool requireTargetPlacement)
    {
        if (!IsHostCurrent(context) || _target.IsDisposed ||
            _menuBarHeader && (_target is not Button header || !context.MainCoordinator.IsMenuBarHeaderEligible(header)) ||
            _target.AttachmentVersion != _targetAttachment || !IsOpeningPointerFocusCurrent(context)) return false;
        if (_opening && !_openingActivationCompleted && context.ValidateOpeningActivation is { } validateActivation &&
            (!validateActivation() || !IsOpeningPointerFocusCurrent(context))) return false;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (_opening && (facts.NativeGestureActive || facts.NativeInputBlocked)) return false;
        if (requireFocus && !facts.KeyboardFocused) return false;
        if (requireFocus && !IsOpeningFocusCurrent(context)) return false;
        if (!IsHostCurrent(context) || _target.IsDisposed || _target.AttachmentVersion != _targetAttachment) return false;
        if (requireTargetPlacement)
        {
            if (!TryGetTargetPlacement(context.MainCoordinator, out LogicalBounds bounds, out LogicalBounds clip) ||
                !IsOpeningPointerFocusCurrent(context)) return false;
            if (_menuBarHeader && (bounds != _targetBoundsSnapshot || clip != _targetClipSnapshot)) return false;
        }
        if (!IsHostCurrent(context) || _target.IsDisposed || _target.AttachmentVersion != _targetAttachment) return false;
        facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent ||
            facts.GeometryRevision != context.GeometryRevision) return false;
        return IsOpeningPointerFocusCurrent(context) && (!requireFocus || (facts.KeyboardFocused && IsOpeningFocusCurrent(context) &&
            IsHostCurrent(context) && !_target.IsDisposed && _target.AttachmentVersion == _targetAttachment));
    }

    private bool IsOpeningPointerFocusCurrent(MenuOperationContext context)
    {
        if (!_openingPointerFocusCaptured || _openingActivationCompleted) return true;
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        return ReferenceEquals(focus.Control, _savedFocus.Control) && focus.AttachmentVersion == _savedFocus.AttachmentVersion &&
            focus.FocusRevision == _openingFocusRevision;
    }

    private bool IsOpeningFocusCurrent(MenuOperationContext context)
    {
        var focus = context.MainCoordinator.CaptureKeyboardFocus();
        bool targetFocusCurrent = context.ValidateOpeningFocus?.Invoke(focus.Control, focus.AttachmentVersion) ??
            ReferenceEquals(focus.Control, _target) && focus.AttachmentVersion == _targetAttachment;
        return targetFocusCurrent &&
            focus.FocusRevision == _openingFocusRevision && focus.InputRevision == _openingInputRevision &&
            context.MainCoordinator.InteractionGeneration == _openingInteractionGeneration;
    }

    internal void RememberConsumedRelease(MenuPointerButton button) => _consumedReleases.Add(button);
    internal bool ConsumeMatchingRelease(MenuPointerButton button)
    {
        bool consumed = _consumedReleases.Remove(button);
        if (consumed && _pressedButton == button) { _pressedButton = null; _pressedPane = null; }
        return consumed;
    }
    internal bool HasConsumedRelease(MenuPointerButton button) => _consumedReleases.Contains(button);
    internal bool HasConsumedReleases => _consumedReleases.Count > 0;
    internal bool HasTrackedPointerPress => _pressedPane is not null && _pressedButton is { Kind: MenuPointerButtonKind.Left };
    internal void CancelConsumedReleases() => _consumedReleases.Clear();
    internal void CancelActions()
    {
        _actions = [];
        _childActions = [];
        _pendingPointerAction = -1;
        _childPendingPointerAction = -1;
        _consumedReleases.Clear();
    }

    private void ClearOwnership()
    {
        Action? retireOpening = RetireOpening;
        RetireOpening = null;
        IsOpeningSourceCurrent = null;
        retireOpening?.Invoke();
        if (_suspension is { } receipt) receipt.Coordinator.ClearMenuSuspension(receipt);
        _targetAttachment = 0;
        _geometryRevision = 0;
        _openingFocusRevision = 0;
        _openingInputRevision = 0;
        _openingInteractionGeneration = 0;
        _openingPointerFocusCaptured = false;
        _targetBoundsSnapshot = default;
        _targetClipSnapshot = default;
        _placementBounds = default;
        _savedFocus = default;
        _mainCoordinator = null;
        _operation = null;
        _suspension = null;
    }

    private void ClearActiveState()
    {
        ReleaseMenuSnapshot();
        ClearOwnership();
        _busy = false;
        _opening = false;
        _openingActivationCompleted = false;
        _cancelRequested = false;
    }

    private void ReleaseMenuSnapshot()
    {
        _actions = [];
        _childActions = [];
        _themeSnapshot = [];
        _authorSnapshot = [];
        _pendingPointerAction = -1;
        _childPendingPointerAction = -1;
    }

    internal ContextMenuSession(UiElement target, Func<(UiElement? Control, long AttachmentVersion), MenuAction[]> actionSupplier,
        Func<IReadOnlyList<StyleSheet>?> themeSupplier, Func<IReadOnlyList<StyleSheet>?> authorSupplier,
        Action changed, PlainTextPreparer? prepareText = null,
        TextContentMeasurer? measureText = null, bool menuBarHeader = false,
        long targetRegistrationId = 0, bool tabContinuesFocus = false)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _menuBarHeader = menuBarHeader;
        _tabContinuesFocus = tabContinuesFocus;
        _targetRegistrationId = targetRegistrationId;
        _actionSupplier = actionSupplier ?? throw new ArgumentNullException(nameof(actionSupplier));
        _themeSupplier = themeSupplier ?? throw new ArgumentNullException(nameof(themeSupplier));
        _authorSupplier = authorSupplier ?? throw new ArgumentNullException(nameof(authorSupplier));
        _changed = changed;
        _prepareText = prepareText;
        _measureText = measureText;
        _themeSnapshot = [];
        _authorSnapshot = [];
    }

    private bool Open(LogicalBounds content, LogicalBounds placement, double x, double y)
    {
        if (_actions.Length == 0) return false;
        if (!MenuMetrics.TryCapture(content, _themeSnapshot, _authorSnapshot, out MenuMetrics metrics)) return false;
        _menuMetrics = metrics;
        if (!TryCalculatePaneSize(placement, _actions, metrics, out double width, out double height, out double contentHeight)) return false;
        double left = Math.Clamp(x, placement.X, placement.Right - width);
        double top = Math.Clamp(y, placement.Y, placement.Bottom - height);
        Bounds = new LogicalBounds(left, top, width, height);
        _root = new UiRoot();
        _root.AddClass("gubb-popup");
        _root.AddClass("gubb-context-menu-popup");
        if (_themeSnapshot.Count > 0) _root.AddClass("gubb-popup-themed");
        _root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. _themeSnapshot]);
        _root.SetStyleSheets(_authorSnapshot);
        _root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var pane = AddPane(_root, width, height, contentHeight, metrics);
        _viewport = pane.Viewport;
        _column = pane.Column;
        _scrollBar = pane.ScrollBar;
        _buttons = new Control[_actions.Length];
        AddPaneRows(_column, _buttons, _actions, pane.InnerWidth, metrics, showSubmenuChevron: true,
            button => _pendingPointerAction = Array.IndexOf(_buttons, button));
        ControlCoordinator controls = new(_root, _changed, prepareText: _prepareText, measureText: _measureText,
            styleViewport: content);
        _controls = controls;
        controls.SetShowFocusCues(_mainCoordinator?.ShowFocusCues == true);
        controls.Update(Bounds);
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        _selected = Array.FindIndex(_actions, item => item.Enabled);
        unchecked { _selectionRevision++; }
        if (_selected >= 0) controls.RevealAndSetKeyboardTarget(_buttons[_selected]);
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        ApplySelectionStyle();
        if (!ReferenceEquals(_controls, controls) || !OpeningIsCurrent()) return false;
        controls.SetKeyboardFocus(true);
        return ReferenceEquals(_controls, controls) && OpeningIsCurrent();
    }

    private static bool TryCalculatePaneSize(LogicalBounds content, MenuAction[] actions, MenuMetrics metrics,
        out double width, out double height, out double contentHeight)
    {
        contentHeight = 0;
        width = Math.Min(metrics.PreferredPaneWidth, content.Width);
        foreach (MenuAction action in actions)
        {
            double rowHeight = action.IsSeparator ? metrics.SeparatorHeight : metrics.RowStride;
            contentHeight += rowHeight;
            if (!double.IsFinite(contentHeight))
            {
                height = 0;
                return false;
            }
        }

        height = Math.Min(contentHeight + metrics.PanePadding.Vertical + metrics.PaneBorderVertical, content.Height);
        return !(width <= metrics.PaneBorderHorizontal || height < metrics.RowStride + metrics.PanePadding.Vertical + metrics.PaneBorderVertical);
    }

    private static void AddPaneRows(UiElement column, Control[] rows, MenuAction[] actions, double innerWidth, MenuMetrics metrics,
        bool showSubmenuChevron, Action<Button> onClick)
    {
        for (int i = 0; i < actions.Length; i++)
        {
            MenuAction action = actions[i];
            bool isSubmenu = showSubmenuChevron && action.IsSubmenu;
            Control row = action.IsSeparator ? new MenuSeparatorControl(metrics) : new MenuItemControl(action.Label, isSubmenu);
            double rowInset = Math.Min(OrdinaryRowHorizontalInset, innerWidth / 2);
            if (row is MenuItemControl button)
            {
                button.SetFrameworkThemeFace(false);
                button.IsEnabled = action.Enabled;
                button.CheckState = action.IsCheckable || action.IsChecked ? action.IsChecked : null;
                if (isSubmenu) button.AddClass("menu-submenu");
                button.DividerPosition = metrics.DividerPosition is { } panePosition
                    ? panePosition - rowInset
                    : null;
                button.OwnerClick += (_, _) => onClick(button);
            }
            row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(innerWidth));
            row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(action.IsSeparator
                ? metrics.SeparatorHeight
                : metrics.ButtonFaceHeight));
            row.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
            row.LocalStyle.Set(LayoutProperties.MarginLeft, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginRight, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginTop, 0d);
            row.LocalStyle.Set(LayoutProperties.MarginBottom, action.IsSeparator ? 0d : metrics.RowStride - metrics.ButtonFaceHeight);
            row.LocalStyle.Set(LayoutProperties.PaddingLeft, action.IsSeparator ? metrics.SeparatorLeftInset : rowInset);
            row.LocalStyle.Set(LayoutProperties.PaddingRight, action.IsSeparator ? metrics.SeparatorRightInset : rowInset);
            row.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            row.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            row.AddClass(action.IsSeparator ? "menu-separator" : "menu-item");
            rows[i] = row;
            column.AddChild(row);
        }
    }

    private static (ScrollViewport Viewport, UiElement Column, ScrollBar? ScrollBar, double InnerWidth) AddPane(
        UiRoot root, double width, double height, double contentHeight, MenuMetrics metrics)
    {
        bool overflows = contentHeight > height - metrics.PanePadding.Vertical - metrics.PaneBorderVertical;
        (PopupInsets padding, double innerWidth, double scrollbarWidth) = CalculatePaneWidths(width, overflows, metrics);
        var viewport = new ScrollViewport();
        var column = new UiElement();
        ScrollBar? scrollBar = overflows && scrollbarWidth > 0 ? new ScrollBar(viewport) : null;
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - metrics.PanePadding.Vertical - metrics.PaneBorderVertical));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        column.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        if (scrollBar is not null)
        {
            scrollBar.AddClass("gubb-popup-scrollbar");
            scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(scrollbarWidth));
            scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height - metrics.PanePadding.Vertical - metrics.PaneBorderVertical));
        }
        var grid = new UiElement();
        grid.AddClass("gubb-context-menu-pane");
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Grid);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        grid.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        grid.LocalStyle.Set(LayoutProperties.PaddingLeft, padding.Left);
        grid.LocalStyle.Set(LayoutProperties.PaddingRight, padding.Right);
        grid.LocalStyle.Set(LayoutProperties.PaddingTop, padding.Top);
        grid.LocalStyle.Set(LayoutProperties.PaddingBottom, padding.Bottom);
        grid.LocalStyle.Set(LayoutProperties.GridTemplateColumns, scrollBar is null
            ? new GridTrackList(GridTrack.Pixels(innerWidth))
            : new GridTrackList(GridTrack.Pixels(innerWidth), GridTrack.Pixels(scrollbarWidth)));
        root.AddChild(grid);
        grid.AddChild(viewport);
        if (scrollBar is not null) grid.AddChild(scrollBar);
        viewport.AddChild(column);
        return (viewport, column, scrollBar, innerWidth);
    }

    private static (PopupInsets Padding, double InnerWidth, double ScrollbarWidth) CalculatePaneWidths(double width, bool reserveScrollbar, MenuMetrics metrics)
    {
        double contentWidth = Math.Max(0, width - metrics.PaneBorderHorizontal);
        double minimumViewportWidth = Math.Min(1, contentWidth);
        PopupInsets padding = metrics.PanePadding.FitWidth(Math.Max(0, contentWidth - minimumViewportWidth));
        if (!reserveScrollbar) return (padding, Math.Max(minimumViewportWidth, contentWidth - padding.Horizontal), 0);
        double preferredScrollbarWidth = metrics.ScrollbarWidth;
        double innerWidth = Math.Max(minimumViewportWidth, contentWidth - padding.Horizontal - Math.Min(preferredScrollbarWidth,
            Math.Max(0, contentWidth - padding.Horizontal - minimumViewportWidth)));
        double scrollbarWidth = Math.Max(0, contentWidth - padding.Horizontal - innerWidth);
        return (padding, innerWidth, scrollbarWidth);
    }

    private bool OpenSubmenu(int index, OverlayHostFacts facts)
    {
        if (_busy || !IsOpen || _childControls is not null || (uint)index >= (uint)_actions.Length ||
            !_actions[index].Enabled || _actions[index].Children is not { Length: > 0 } children ||
            _controls is not { } parentControls || _operation is not { } operation ||
            !parentControls.TryGetDisplayPlacement(_buttons[index], out LogicalBounds row, out LogicalBounds clip)) return false;
        long version = _sessionVersion;
        MenuMetrics metrics = _menuMetrics!.Value;
        bool showFocusCues = parentControls.ShowFocusCues;
        MenuAction[] rootItems = _actions;
        Control[] rootButtons = _buttons;
        int priorSelected = _selected;
        long selectionRevision = _selectionRevision;
        if (!ReferenceEquals(_operation, operation) || !IsHostCurrent(operation) || !facts.HostAlive ||
            !facts.AcceptingInput || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked ||
            !ReferenceEquals(_controls, parentControls) || !ReferenceEquals(_actions, rootItems) ||
            !ReferenceEquals(_buttons, rootButtons) || _selected != priorSelected || _selectionRevision != selectionRevision) return false;
        double visibleTop = Math.Max(row.Y, clip.Y), visibleBottom = Math.Min(row.Bottom, clip.Bottom);
        double visibleLeft = Math.Max(row.X, clip.X), visibleRight = Math.Min(row.Right, clip.Right);
        if (visibleBottom <= visibleTop || visibleRight <= visibleLeft) return false;
        LogicalBounds content = operation.ContentBounds;
        LogicalBounds placement = _placementBounds;
        if (!TryCalculatePaneSize(new LogicalBounds(content.X, placement.Y, content.Width, placement.Height),
            children, metrics, out double width, out double height, out double contentHeight)) return false;
        double left = Bounds.Right + width <= content.Right ? Bounds.Right : Bounds.X - width;
        left = Math.Clamp(left, content.X, content.Right - width);
        double top = Math.Clamp(visibleTop, placement.Y, placement.Bottom - height);

        UiRoot? createdRoot = null;
        ControlCoordinator? createdControls = null;
        bool published = false;
        bool opened = false;
        _busy = true;
        try
        {
            var root = createdRoot = new UiRoot();
            root.AddClass("gubb-popup");
            root.AddClass("gubb-context-menu-popup");
            if (_themeSnapshot.Count > 0) root.AddClass("gubb-popup-themed");
            root.SetThemeStyleSheets([MenuFallbackTheme.Sheet, .. _themeSnapshot]);
            root.SetStyleSheets(_authorSnapshot);
            root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            var pane = AddPane(root, width, height, contentHeight, metrics);
            ScrollViewport viewport = pane.Viewport;
            UiElement column = pane.Column;
            ScrollBar? scrollBar = pane.ScrollBar;
            Control[] buttons = new Control[children.Length];
            AddPaneRows(column, buttons, children, pane.InnerWidth, metrics, showSubmenuChevron: false,
                button => _childPendingPointerAction = Array.IndexOf(_childButtons, button));
            var controls = createdControls = new ControlCoordinator(root, _changed, prepareText: _prepareText,
                measureText: _measureText, styleViewport: content);
            _childRoot = root; _childControls = controls; _childViewport = viewport; _childColumn = column;
            _childScrollBar = scrollBar; _childButtons = buttons; _childActions = children; _childBounds = new(left, top, width, height);
            published = true;
            _childSelected = Array.FindIndex(children, item => item.Enabled);
            unchecked { _selectionRevision++; }
            controls.Update(_childBounds);
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            if (_childSelected >= 0 && !controls.RevealAndSetKeyboardTarget(buttons[_childSelected])) return false;
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            ApplyChildSelectionStyle();
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            controls.SetKeyboardFocus(true);
            _mainCoordinator?.SetShowFocusCues(show: false);
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            parentControls.SetShowFocusCues(show: false);
            if (!ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation)) return false;
            controls.SetShowFocusCues(showFocusCues);
            opened = ChildOpeningCurrent(version, root, controls, parentControls, rootItems, rootButtons, index, priorSelected, operation);
            if (opened)
            {
                if (_childGeneration == long.MaxValue) { opened = false; return false; }
                _childGeneration++;
                _childOpenerIndex = index;
            }
            return opened;
        }
        finally
        {
            bool ownsTransition = _sessionVersion == version && ReferenceEquals(_controls, parentControls) &&
                ReferenceEquals(_operation, operation);
            if (ownsTransition)
            {
                try
                {
                    if (!opened)
                    {
                        if (published && createdRoot is not null)
                            RetireChildPane(createdRoot, createdControls);
                        else
                            DisposePane(createdControls, createdRoot);
                    }
                }
                finally
                {
                    if (_sessionVersion == version && ReferenceEquals(_controls, parentControls) &&
                        ReferenceEquals(_operation, operation) && _busy)
                    {
                        bool cancel = _cancelRequested || _disposed;
                        _busy = false;
                        if (cancel)
                            Dismiss(operation, restoreSavedControl: !_disposed, expectedSessionVersion: version);
                    }
                }
            }
        }
    }

    private bool ChildOpeningCurrent(long version, UiRoot root, ControlCoordinator controls, ControlCoordinator parentControls,
        MenuAction[] rootItems, Control[] rootButtons, int opener, int priorSelected, MenuOperationContext operation) =>
        _sessionVersion == version && ReferenceEquals(_childRoot, root) && ReferenceEquals(_childControls, controls) &&
        ReferenceEquals(_controls, parentControls) && ReferenceEquals(_actions, rootItems) && ReferenceEquals(_buttons, rootButtons) &&
        _selected == priorSelected && _busy && !_cancelRequested && !_disposed &&
        ReferenceEquals(_operation, operation) && _actions[opener].Enabled && IsHostCurrent(operation);

    private bool OpeningIsCurrent() => _busy && _opening && !_cancelRequested && _operation is { } operation && IsCurrent(operation, false, false);

    private bool UpdateOpenOverlay(LogicalBounds content, LogicalBounds placement, ControlCoordinator controls, long sessionVersion,
        Func<bool> stillOwnsOverlay)
    {
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        MenuOperationContext? operation = _operation;
        double priorScroll = _viewport?.ScrollOffsetForLayout ?? 0;
        controls.Update(Bounds);
        if (_viewport is not null && priorScroll != _viewport.ScrollOffsetForLayout) CloseSubmenu(restoreParentFocus: false);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        if (_childControls is { } childControls)
        {
            childControls.Update(_childBounds);
            if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_childControls, childControls) ||
                _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        }
        if (operation is null) return false;
        bool hostCurrent = IsHostCurrent(operation);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay() || !hostCurrent) return false;
        using (controls.CapturePopup(content)) { }
        if (_childControls is { } capturedChild)
        {
            using (capturedChild.CapturePopup(content)) { }
            if (!ReferenceEquals(_childControls, capturedChild) || !stillOwnsOverlay()) return false;
        }
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay()) return false;
        hostCurrent = IsHostCurrent(operation);
        if (!ReferenceEquals(_controls, controls) || _sessionVersion != sessionVersion || !stillOwnsOverlay() || !hostCurrent) return false;
        if (Bounds.X < content.X || Bounds.Right > content.Right || Bounds.Y < placement.Y || Bounds.Bottom > placement.Bottom)
            return false;
        if (_childControls is not null && (_childBounds.X < content.X || _childBounds.Right > content.Right ||
            _childBounds.Y < placement.Y || _childBounds.Bottom > placement.Bottom)) return false;
        return true;
    }

    internal bool Contains(double x, double y) => IsOpen &&
        (_childControls is not null && _childBounds.Contains(x, y) || Bounds.Contains(x, y));

    internal MenuRouteResult RouteKey(MenuKeyInput key, bool repeat, OverlayHostFacts facts)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        if (!facts.KeyboardFocused || facts.NativeGestureActive || !facts.MainCoordinatorCurrent)
            return new(MenuRoute.Consumed);
        SetInputCueModality(show: true);
        if (_disposed || !IsOpen) return new(MenuRoute.Consumed);
        if (_childControls is not null && !repeat && key is (MenuKeyInput.Left or MenuKeyInput.Escape))
        {
            CloseSubmenu(restoreParentFocus: true);
            return new(MenuRoute.Consumed);
        }
        if (key == MenuKeyInput.Escape && !repeat) return new(MenuRoute.Dismissed);
        if (key == MenuKeyInput.Tab && !repeat && (_menuBarHeader || _tabContinuesFocus))
            return new(MenuRoute.DismissedContinueNative);
        if (facts.NativeInputBlocked) return new(MenuRoute.Consumed);
        ControlCoordinator? controls = _childControls ?? _controls;
        if (controls?.HasInputInteraction == true) return new(MenuRoute.Consumed);
        if (repeat) return new(MenuRoute.Consumed);
        switch (key)
        {
            case MenuKeyInput.Up:
            case MenuKeyInput.Down:
                if (_childControls is not null) MoveChildSelection(key == MenuKeyInput.Down, facts);
                else MoveSelection(key == MenuKeyInput.Down, facts);
                return new(MenuRoute.Consumed);
            case MenuKeyInput.Left:
                return _menuBarHeader && _childControls is null ? new(MenuRoute.PreviousHeader) : new(MenuRoute.Consumed);
            case MenuKeyInput.Right:
                if (_childControls is null && OpenSubmenu(_selected, facts)) return new(MenuRoute.SubmenuOpened);
                if (_menuBarHeader && _childControls is null && !((uint)_selected < (uint)_actions.Length && _actions[_selected].IsSubmenu))
                    return new(MenuRoute.NextHeader);
                return new(MenuRoute.Consumed);
            case MenuKeyInput.Enter:
                if (_childControls is null && (uint)_selected < (uint)_actions.Length && _actions[_selected].IsSubmenu)
                    return OpenSubmenu(_selected, facts) ? new(MenuRoute.SubmenuOpened) : new(MenuRoute.Consumed);
                if (_childControls is not null)
                {
                    Action? childAction = TakeChildKeyboardActivation();
                    return childAction is null ? new(MenuRoute.Consumed) : new(MenuRoute.Invoke, childAction, _sessionVersion);
                }
                Action? action = TakeKeyboardActivation();
                return action is null ? new(MenuRoute.Consumed) : new(MenuRoute.Invoke, action, _sessionVersion);
            default:
                return new(MenuRoute.Consumed);
        }
    }

    private bool MoveChildSelection(bool down, OverlayHostFacts facts)
    {
        if (_busy || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked ||
            !facts.MainCoordinatorCurrent || _childControls is not { } controls || _childSelected < 0) return true;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int prior = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuOperationContext? operation = _operation;
        int candidate = _childSelected;
        for (int i = 0; i < actions.Length; i++)
        {
            candidate = Math.Clamp(candidate + (down ? 1 : -1), 0, actions.Length - 1);
            if (actions[candidate].Enabled)
            {
                if (operation is null || !controls.RevealAndSetKeyboardTarget(buttons[candidate])) return true;
                if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                    !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != prior ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation) || !IsHostCurrent(operation)) return true;
                _childSelected = candidate;
                unchecked { _selectionRevision++; }
                long selectedRevision = _selectionRevision;
                ApplyChildSelectionStyle();
                if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                    !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation) || !IsHostCurrent(operation)) return true;
                break;
            }
            if (candidate == 0 || candidate == actions.Length - 1) break;
        }
        return true;
    }

    private Action? TakeChildKeyboardActivation()
    {
        if (_busy || _childControls is not { } controls || (uint)_childSelected >= (uint)_childActions.Length ||
            !_childActions[_childSelected].Enabled || _childActions[_childSelected].Invoke is not { } action ||
            _operation is not { } operation) return null;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int selected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        Control button = buttons[selected];
        bool SnapshotCurrent() => ReferenceEquals(_childControls, controls) && ReferenceEquals(_childButtons, buttons) &&
            ReferenceEquals(_childActions, actions) && _childSelected == selected && _sessionVersion == version &&
            _selectionRevision == selectionRevision && ReferenceEquals(_operation, operation) && !_busy;
        if (!controls.RevealAndSetKeyboardTarget(button) || !SnapshotCurrent()) return null;
        bool hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent()) return null;
        OverlayHostFacts facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        Control? focused = controls.CaptureKeyboardFocus().Control as Control;
        facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent() || !ReferenceEquals(focused, button)) return null;
        return action;
    }

    internal MenuRouteResult RoutePointerPress(MenuOperationContext context, MenuPointerButton button, double x, double y)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent) return new(MenuRoute.Consumed);
        SetInputCueModality(show: false);
        if (_disposed || !IsOpen) return new(MenuRoute.Consumed);
        ControlCoordinator? controls = _childControls is not null && _childBounds.Contains(x, y) ? _childControls : _controls;
        if (Contains(x, y))
        {
            if (button.Kind == MenuPointerButtonKind.Left)
            {
                long version = _sessionVersion;
                bool separator = IsSeparatorAt(x, y, controls);
                bool hostCurrent = IsHostCurrent(context);
                bool paneCurrent = ReferenceEquals(controls, _controls) || ReferenceEquals(controls, _childControls);
                if (!hostCurrent || !paneCurrent || version != _sessionVersion || !IsOpen)
                    return new(MenuRoute.Consumed);
                if (separator) return new(MenuRoute.Consumed);
            }
            if (button.Kind == MenuPointerButtonKind.Left && controls is not null)
            {
                _pressedPane = controls;
                _pressedButton = button;
                if (ReferenceEquals(controls, _controls))
                {
                    CloseSubmenu(restoreParentFocus: false);
                    _pendingPointerAction = -1;
                }
                else _childPendingPointerAction = -1;
                double priorParentScroll = ReferenceEquals(controls, _controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : 0;
                controls.PointerPressed(x, y);
                if ((!ReferenceEquals(_controls, controls) && !ReferenceEquals(_childControls, controls)) || !IsOpen || !IsHostCurrent(context)) return new(MenuRoute.Consumed);
                if (ReferenceEquals(controls, _controls))
                {
                    if (_viewport is not null && priorParentScroll != _viewport.ScrollOffsetForLayout)
                        CloseSubmenu(restoreParentFocus: false);
                    SyncSelectionFromFocus();
                }
                else SyncChildSelectionFromFocus(controls);
            }
            return new(MenuRoute.Consumed);
        }
        bool insideContent = context.ContentBounds.Contains(x, y);
        if (insideContent) _consumedReleases.Add(button);
        return new(insideContent ? MenuRoute.Dismissed : MenuRoute.DismissedContinueNative);
    }

    private bool IsSeparatorAt(double x, double y, ControlCoordinator? controls)
    {
        if (controls is null) return false;
        Control[] buttons = ReferenceEquals(controls, _childControls) ? _childButtons : _buttons;
        MenuAction[] actions = ReferenceEquals(controls, _childControls) ? _childActions : _actions;
        for (int i = 0; i < actions.Length; i++)
            if (actions[i].IsSeparator && controls.TryGetDisplayPlacement(buttons[i], out LogicalBounds bounds, out LogicalBounds clip) &&
                bounds.Contains(x, y) && clip.Contains(x, y)) return true;
        return false;
    }

    internal MenuRouteResult RoutePointerRelease(MenuOperationContext context, MenuPointerButton button, double x, double y)
    {
        if (_busy) return new(MenuRoute.Consumed);
        if (!IsOpen) return new(MenuRoute.ContinueContent);
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!facts.HostAlive || !facts.AcceptingInput || !facts.MainCoordinatorCurrent) return new(MenuRoute.Consumed);
        bool ownsRelease = _pressedButton == button && _pressedPane is not null;
        ControlCoordinator? controls = ownsRelease ? _pressedPane : null;
        if (!ownsRelease) return new(MenuRoute.Consumed);
        if (button.Kind == MenuPointerButtonKind.Left && controls?.HasMouseInteraction == true)
        {
            double priorParentScroll = ReferenceEquals(controls, _controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : 0;
            controls.PointerReleased(x, y);
            if ((!ReferenceEquals(_controls, controls) && !ReferenceEquals(_childControls, controls)) || !IsOpen || !IsHostCurrent(context)) return new(MenuRoute.Consumed);
            if (ReferenceEquals(controls, _controls) && _viewport is not null && priorParentScroll != _viewport.ScrollOffsetForLayout)
                CloseSubmenu(restoreParentFocus: false);
            if (ReferenceEquals(_pressedPane, controls) && _pressedButton == button)
            { _pressedPane = null; _pressedButton = null; }
            Action? action = ReferenceEquals(controls, _childControls) ? TakeChildPointerActivation() : TakePointerActivation();
            if (action is not null) return new(MenuRoute.Invoke, action, _sessionVersion);
            int submenu = ReferenceEquals(controls, _controls) ? TakePointerSubmenu() : -1;
            if (submenu >= 0 && OpenSubmenu(submenu, facts))
                return new(MenuRoute.SubmenuOpened);
        }
        if (ownsRelease && ReferenceEquals(_pressedPane, controls) && _pressedButton == button)
        { _pressedPane = null; _pressedButton = null; }
        return new(MenuRoute.Consumed);
    }

    private bool MoveSelection(bool down, OverlayHostFacts facts)
    {
        if (_busy || !facts.KeyboardFocused || facts.NativeGestureActive || facts.NativeInputBlocked || !facts.MainCoordinatorCurrent) return true;
        ControlCoordinator? controls = _controls;
        if (controls is null || _selected < 0) return true;
        int candidate = _selected;
        for (int i = 0; i < _actions.Length; i++)
        {
            candidate = Math.Clamp(candidate + (down ? 1 : -1), 0, _actions.Length - 1);
            if (_actions[candidate].Enabled)
            {
                Control[] buttons = _buttons;
                MenuAction[] actions = _actions;
                long version = _sessionVersion;
                int priorSelection = _selected;
                long selectionRevision = _selectionRevision;
                MenuOperationContext? operation = _operation;
                double priorScroll = _viewport?.ScrollOffsetForLayout ?? 0;
                if (operation is null || !controls.RevealAndSetKeyboardTarget(buttons[candidate])) return true;
                if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != priorSelection ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return true;
                if (_viewport is not null && priorScroll != _viewport.ScrollOffsetForLayout)
                    CloseSubmenu(restoreParentFocus: false);
                bool hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != priorSelection ||
                    _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return true;
                _selected = candidate;
                unchecked { _selectionRevision++; }
                long selectedRevision = _selectionRevision;
                ApplySelectionStyle();
                if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation)) return true;
                hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_controls, controls) || !ReferenceEquals(_buttons, buttons) ||
                    !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selected != candidate ||
                    _selectionRevision != selectedRevision || !ReferenceEquals(_operation, operation)) return true;
                break;
            }
            if (candidate == 0 || candidate == _actions.Length - 1) break;
        }
        return true;
    }

    private void SyncSelectionFromFocus()
    {
        if (_busy) return;
        ControlCoordinator? controls = _controls;
        if (controls is null) return;
        Control? focused = controls.CaptureKeyboardFocus().Control as Control;
        if (!ReferenceEquals(_controls, controls) || _operation is not { } operation || !IsHostCurrent(operation)) return;
        int index = Array.FindIndex(_buttons, button => ReferenceEquals(button, focused));
        if (index >= 0 && _actions[index].Enabled && index != _selected)
        { _selected = index; unchecked { _selectionRevision++; } ApplySelectionStyle(); }
    }

    private void SyncChildSelectionFromFocus(ControlCoordinator controls)
    {
        if (_busy || !ReferenceEquals(_childControls, controls) || _operation is not { } operation) return;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int priorSelected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        Control? focused = controls.CaptureKeyboardFocus().Control as Control;
        if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
            !ReferenceEquals(_childActions, actions) || _childSelected != priorSelected ||
            _sessionVersion != version || _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
        int index = Array.FindIndex(buttons, button => ReferenceEquals(button, focused));
        if (index < 0 || !actions[index].Enabled || index == priorSelected) return;
        if (!IsHostCurrent(operation) || !ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
            !ReferenceEquals(_childActions, actions) || _childSelected != priorSelected ||
            _sessionVersion != version || _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
        _childSelected = index;
        unchecked { _selectionRevision++; }
        ApplyChildSelectionStyle();
    }

    internal void PointerMoved(double x, double y)
    {
        if (_busy) return;
        ControlCoordinator? controls = _pressedPane?.HasMouseInteraction == true ? _pressedPane :
            _childControls is not null && _childBounds.Contains(x, y) ? _childControls : _controls;
        _lastPointerCoordinator = controls;
        if (controls is null) return;
        if (_operation is not { } operation || !IsHostCurrent(operation)) return;
        if (ReferenceEquals(controls, _childControls))
        {
            controls.PointerMoved(x, y);
            SyncChildSelectionFromFocus(controls);
            return;
        }
        double beforeScroll = _viewport?.ScrollOffsetForLayout ?? 0;
        Control[] buttons = _buttons;
        controls.PointerMoved(x, y);
        if (_viewport is not null && beforeScroll != _viewport.ScrollOffsetForLayout) { CloseSubmenu(restoreParentFocus: false); return; }
        if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !IsHostCurrent(operation) || controls.HasMouseInteraction) return;

        for (int i = 0; i < buttons.Length; i++)
        {
            Control button = buttons[i];
            if (!_actions[i].Enabled || !controls.TryGetDisplayPlacement(button, out LogicalBounds bounds, out LogicalBounds clip)) continue;
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !IsHostCurrent(operation)) return;
            if (!bounds.Contains(x, y) || !clip.Contains(x, y)) continue;
            if (i == _selected)
            {
                if (_childControls is null && _actions[i].IsSubmenu)
                    OpenHoveredSubmenuIfCurrent(controls, buttons, _actions, i, x, y, operation);
                return;
            }

            MenuAction[] actions = _actions;
            long version = _sessionVersion;
            long selectionRevision = _selectionRevision;
            int priorSelection = _selected;
            Control? focused = controls.CaptureKeyboardFocus().Control as Control;
            bool focusChanged = !ReferenceEquals(focused, button);
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                _sessionVersion != version || _selectionRevision != selectionRevision || _selected != priorSelection ||
                !ReferenceEquals(_operation, operation)) return;
            bool hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                _sessionVersion != version || _selectionRevision != selectionRevision || _selected != priorSelection ||
                !ReferenceEquals(_operation, operation)) return;
            bool targeted = controls.SetKeyboardTarget(button);
            if (!targeted || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selectionRevision != selectionRevision ||
                _selected != priorSelection || !ReferenceEquals(_operation, operation)) return;
            hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, actions) || _sessionVersion != version || _selectionRevision != selectionRevision ||
                _selected != priorSelection || !ReferenceEquals(_operation, operation)) return;
            _selected = i;
            unchecked { _selectionRevision++; }
            if (_childControls is not null) CloseSubmenu(restoreParentFocus: false);
            long postStyleSelectionRevision = _selectionRevision;
            long postStyleVersion = _sessionVersion;
            MenuAction[] currentActions = _actions;
            ApplySelectionStyle();
            if (_controls != controls || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, currentActions) ||
                _sessionVersion != postStyleVersion || _selectionRevision != postStyleSelectionRevision ||
                _selected != i || !ReferenceEquals(_operation, operation)) return;
            hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || _controls != controls || !ReferenceEquals(_buttons, buttons) ||
                !ReferenceEquals(_actions, currentActions) || _sessionVersion != postStyleVersion ||
                _selectionRevision != postStyleSelectionRevision || _selected != i || !ReferenceEquals(_operation, operation)) return;
            if (!focusChanged) _changed();
            if (_childControls is null && currentActions[i].IsSubmenu)
                OpenHoveredSubmenuIfCurrent(controls, buttons, currentActions, i, x, y, operation);
            return;
        }
    }

    private void OpenHoveredSubmenuIfCurrent(ControlCoordinator controls, Control[] buttons, MenuAction[] actions,
        int index, double x, double y, MenuOperationContext operation)
    {
        if ((uint)index >= (uint)actions.Length || !actions[index].Enabled || !actions[index].IsSubmenu ||
            _busy || _childControls is not null || _selected != index || controls.HasMouseInteraction ||
            _pressedPane?.HasMouseInteraction == true || !ReferenceEquals(_controls, controls) ||
            !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
            !ReferenceEquals(_operation, operation)) return;

        OverlayHostFacts facts = operation.ReadHostFacts();
        if (_busy || _childControls is not null || _selected != index || controls.HasMouseInteraction ||
            _pressedPane?.HasMouseInteraction == true || !ReferenceEquals(_controls, controls) ||
            !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
            !ReferenceEquals(_operation, operation) ||
            !controls.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _) ||
            !ReferenceEquals(hit, buttons[index])) return;

        OpenSubmenu(index, facts);
    }

    internal bool RouteWheel(MenuOperationContext context, double x, double y, double dx, double dy, bool shift)
    {
        if (_busy) return true;
        if (!IsOpen) return false;
        long version = _sessionVersion;
        ControlCoordinator? controls = _controls;
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        unchecked { _selectionRevision++; }
        long wheelRevision = _selectionRevision;
        bool WheelContinuation() => ReferenceEquals(_controls, controls) && ReferenceEquals(_buttons, buttons) &&
            _sessionVersion == version && _selectionRevision == wheelRevision;
        if (controls is null) return true;
        OverlayHostFacts facts = context.ReadHostFacts();
        if (!WheelContinuation() || !facts.HostAlive || !facts.AcceptingInput || facts.NativeInputBlocked || facts.NativeGestureActive) return true;
        bool hostCurrent = IsHostCurrent(context);
        if (!WheelContinuation() || !hostCurrent || !Observe(context, WheelContinuation) || !WheelContinuation() ||
            !ReferenceEquals(_actions, actions)) return true;
        ControlCoordinator? pane = _childControls is not null && _childBounds.Contains(x, y) ? _childControls : controls;
        if (!(ReferenceEquals(pane, controls) ? Bounds : _childBounds).Contains(x, y)) return true;
        _pendingPointerAction = -1;
        facts = context.ReadHostFacts();
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions) || !facts.HostAlive || !facts.AcceptingInput ||
            facts.NativeInputBlocked || facts.NativeGestureActive) return true;
        hostCurrent = IsHostCurrent(context);
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions) || !hostCurrent) return true;
        pane.CancelInputAndClearHover();
        if (!WheelContinuation() || !ReferenceEquals(_actions, actions)) return true;
        hostCurrent = IsHostCurrent(context);
        if (!hostCurrent || !WheelContinuation() || !ReferenceEquals(_actions, actions)) return true;
        _pendingPointerAction = -1;
        double priorScroll = ReferenceEquals(pane, controls) ? _viewport?.ScrollOffsetForLayout ?? 0 : _childViewport?.ScrollOffsetForLayout ?? 0;
        pane.PointerWheelDistance(x, y, dx, dy, shift, offerPublic: false);
        double nextScroll = ReferenceEquals(pane, controls) ? _viewport?.ScrollOffsetForLayout ?? priorScroll : _childViewport?.ScrollOffsetForLayout ?? priorScroll;
        if (priorScroll != nextScroll && ReferenceEquals(pane, controls)) CloseSubmenu(restoreParentFocus: false);
        return true;
    }

    internal Action? TakePointerActivation()
    {
        if (_busy) return null;
        int index = _pendingPointerAction;
        if ((uint)index >= (uint)_actions.Length || !_actions[index].Enabled || _actions[index].IsSubmenu) return null;
        _pendingPointerAction = -1;
        return _actions[index].Invoke;
    }

    private int TakePointerSubmenu()
    {
        if (_busy) return -1;
        int index = _pendingPointerAction;
        _pendingPointerAction = -1;
        return (uint)index < (uint)_actions.Length && _actions[index].Enabled && _actions[index].IsSubmenu ? index : -1;
    }

    private Action? TakeChildPointerActivation()
    {
        if (_busy) return null;
        int index = _childPendingPointerAction;
        _childPendingPointerAction = -1;
        return (uint)index < (uint)_childActions.Length && _childActions[index].Enabled ? _childActions[index].Invoke : null;
    }

    private void ApplyChildSelectionStyle()
    {
        ControlCoordinator? controls = _childControls;
        Control[] buttons = _childButtons;
        MenuAction[] actions = _childActions;
        int selected = _childSelected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuOperationContext? operation = _operation;
        if (controls is null || operation is null) return;
        for (int i = 0; i < buttons.Length; i++)
        {
            bool hasClass = buttons[i].Classes.Contains("menu-selected", StringComparer.Ordinal);
            if (i == selected && !hasClass) buttons[i].AddClass("menu-selected");
            else if (i != selected && hasClass) buttons[i].RemoveClass("menu-selected");
            if (!ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) ||
                !ReferenceEquals(_childActions, actions) || _sessionVersion != version || _childSelected != selected ||
                _selectionRevision != selectionRevision || !ReferenceEquals(_operation, operation)) return;
            bool hostCurrent = IsHostCurrent(operation);
            if (!hostCurrent || !ReferenceEquals(_childControls, controls) || !ReferenceEquals(_childButtons, buttons) || !ReferenceEquals(_childActions, actions) ||
                _sessionVersion != version || _childSelected != selected || _selectionRevision != selectionRevision ||
                !ReferenceEquals(_operation, operation)) return;
        }
    }

    private void CloseSubmenu(bool restoreParentFocus)
    {
        ControlCoordinator? childControls = _childControls;
        ControlCoordinator? parentControls = _controls;
        UiRoot? childRoot = _childRoot;
        if (childControls is null && childRoot is null) return;
        bool showFocusCues = childControls?.ShowFocusCues ?? false;
        if (ReferenceEquals(_pressedPane, childControls) && _pressedButton is { Kind: MenuPointerButtonKind.Left } pressed)
            _consumedReleases.Add(pressed);
        RetireChildPane(childRoot, childControls);
        _mainCoordinator?.SetShowFocusCues(showFocusCues);
        if (ReferenceEquals(_controls, parentControls))
            parentControls?.SetShowFocusCues(showFocusCues);
        if (restoreParentFocus && _selected >= 0 && _controls is { } parent && (uint)_selected < (uint)_buttons.Length)
        {
            Control[] buttons = _buttons;
            int selected = _selected;
            long version = _sessionVersion;
            if (parent.RevealAndSetKeyboardTarget(buttons[selected]) && ReferenceEquals(_controls, parent) &&
                ReferenceEquals(_buttons, buttons) && _selected == selected && _sessionVersion == version)
                parent.SetKeyboardFocus(true);
        }
        _changed();
    }

    private void RetireChildPane(UiRoot? root, ControlCoordinator? controls)
    {
        if (!ReferenceEquals(_childRoot, root) || !ReferenceEquals(_childControls, controls)) return;
        _childControls = null; _childRoot = null; _childViewport = null; _childColumn = null; _childScrollBar = null;
        _childButtons = []; _childActions = []; _childSelected = -1; _childPendingPointerAction = -1; _childOpenerIndex = -1;
        if (ReferenceEquals(_lastPointerCoordinator, controls)) _lastPointerCoordinator = null;
        _pendingPointerAction = -1; _childBounds = default;
        if (ReferenceEquals(_pressedPane, controls)) { _pressedPane = null; _pressedButton = null; }
        try { controls?.CancelInputAndClearHover(); }
        finally { DisposePane(controls, root); }
    }

    private static void DisposePane(ControlCoordinator? controls, UiRoot? root)
    {
        try { controls?.Dispose(); }
        finally { root?.Dispose(); }
    }

    internal Action? TakeKeyboardActivation()
    {
        if (_busy) return null;
        if ((uint)_selected >= (uint)_actions.Length || !_actions[_selected].Enabled) return null;
        ControlCoordinator? controls = _controls;
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        int selected = _selected;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        MenuAction selectedAction = actions[selected];
        MenuOperationContext? operation = _operation;
        if (controls is null || operation is null || !controls.RevealAndSetKeyboardTarget(buttons[selected])) return null;
        bool SnapshotCurrent() => ReferenceEquals(_controls, controls) && ReferenceEquals(_buttons, buttons) &&
            ReferenceEquals(_actions, actions) && _selected == selected && _sessionVersion == version &&
            _selectionRevision == selectionRevision && ReferenceEquals(_operation, operation) && !_busy;
        if (!SnapshotCurrent()) return null;
        bool hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent()) return null;
        OverlayHostFacts facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        Control? focused = controls.CaptureKeyboardFocus().Control as Control;
        facts = operation.ReadHostFacts();
        if (!SnapshotCurrent() || !facts.HostAlive || !facts.AcceptingInput || !facts.KeyboardFocused ||
            facts.NativeGestureActive || facts.NativeInputBlocked) return null;
        hostCurrent = IsHostCurrent(operation);
        if (!hostCurrent || !SnapshotCurrent() || !ReferenceEquals(focused, buttons[selected])) return null;
        return selectedAction.Invoke;
    }

    internal ControlFrame? Capture()
    {
        if (_busy && !_opening) return null;
        ControlCoordinator? parent = _controls;
        ControlCoordinator? child = _childControls;
        if (parent is null || _operation is not { } operation) return null;
        long version = _sessionVersion;
        LogicalBounds content = operation.ContentBounds;
        ControlFrame? parentFrame = parent.CapturePopup(content);
        if (parentFrame is null || !ReferenceEquals(_controls, parent) || !ReferenceEquals(_childControls, child) || _sessionVersion != version)
        { parentFrame?.Dispose(); return null; }
        if (child is null) return parentFrame;
        ControlFrame? childFrame;
        try { childFrame = child.CapturePopup(content); }
        catch { parentFrame.Dispose(); throw; }
        if (childFrame is null || !ReferenceEquals(_controls, parent) || !ReferenceEquals(_childControls, child) || _sessionVersion != version)
        {
            try { childFrame?.Dispose(); }
            finally { parentFrame.Dispose(); }
            return null;
        }
        try { return ControlFrame.CombineOwned(parentFrame, childFrame); }
        catch
        {
            try { childFrame.Dispose(); }
            finally { parentFrame.Dispose(); }
            throw;
        }
    }

    private void ApplySelectionStyle()
    {
        Control[] buttons = _buttons;
        MenuAction[] actions = _actions;
        long version = _sessionVersion;
        long selectionRevision = _selectionRevision;
        int selectedIndex = _selected;
        MenuOperationContext? operation = _operation;
        if (operation is null) return;
        for (int i = 0; i < buttons.Length; i++)
        {
            bool selected = i == selectedIndex;
            bool hasClass = buttons[i].Classes.Contains("menu-selected", StringComparer.Ordinal);
            if (selected != hasClass)
            {
                if (selected) buttons[i].AddClass("menu-selected");
                else buttons[i].RemoveClass("menu-selected");
                if (!ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                    _sessionVersion != version || _selectionRevision != selectionRevision || _selected != selectedIndex ||
                    !ReferenceEquals(_operation, operation)) return;
                bool hostCurrent = IsHostCurrent(operation);
                if (!hostCurrent || !ReferenceEquals(_buttons, buttons) || !ReferenceEquals(_actions, actions) ||
                    _sessionVersion != version || _selectionRevision != selectionRevision || _selected != selectedIndex ||
                    !ReferenceEquals(_operation, operation)) return;
            }
        }
    }

    private void RetireOverlay()
    {
        ControlCoordinator? controls = _controls;
        UiRoot? root = _root;
        ControlCoordinator? childControls = _childControls;
        UiRoot? childRoot = _childRoot;
        DetachOverlayState();
        DisposePanes(controls, root, childControls, childRoot);
    }

    private void RetireOverlay(ControlCoordinator? controls, UiRoot? root,
        ControlCoordinator? childControls, UiRoot? childRoot)
    {
        if (!ReferenceEquals(_controls, controls) || !ReferenceEquals(_root, root) ||
            !ReferenceEquals(_childControls, childControls) || !ReferenceEquals(_childRoot, childRoot)) return;
        DetachOverlayState();
        DisposePanes(controls, root, childControls, childRoot);
    }

    private void DetachOverlayState()
    {
        _controls = null; _root = null; _viewport = null; _column = null; _scrollBar = null;
        _buttons = []; _selected = -1; _pendingPointerAction = -1;
        _childControls = null; _childRoot = null; _childViewport = null; _childColumn = null; _childScrollBar = null;
        _childButtons = []; _childActions = []; _childSelected = -1; _childPendingPointerAction = -1;
        _pressedPane = null; _pressedButton = null; _childBounds = default;
    }

    private static void DisposePanes(ControlCoordinator? controls, UiRoot? root, ControlCoordinator? childControls, UiRoot? childRoot)
    {
        try { childControls?.Dispose(); }
        finally
        {
            try { childRoot?.Dispose(); }
            finally
            {
                try { controls?.Dispose(); }
                finally { root?.Dispose(); }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _cancelRequested = true;
        CancelActions();
        if (_busy) return;
        _busy = true;
        try { RetireOverlay(); }
        finally
        {
            ClearOwnership();
            ReleaseMenuSnapshot();
            _opening = false;
            _busy = false;
            CancelConsumedReleases();
        }
    }
}

internal static class MenuFallbackTheme
{
    private static readonly Lazy<StyleSheet> Cached = new(Load);
    internal static StyleSheet Sheet => Cached.Value;

    private static StyleSheet Load()
    {
        const string resourceName = "Gubb.Themes.ContextMenuFallback.gubb";
        using var stream = typeof(MenuFallbackTheme).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The context-menu fallback resource '{resourceName}' is missing.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }
}
